using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class InputManager : MonoBehaviour
{
    public static bool left = false;
    public static bool right = false;
    public static bool enter = false;
    public static bool jump = false;
    public static bool forward = false;
    public static bool backward = false;
    public static bool mouseClicked = false;


    private bool leftButton = false;
    private bool rightButton = false;
    private bool forwardButton = false;
    private bool backwardButton = false;
    private bool enterButton = false;
    private bool jumpButton = false;
    private bool mouseButton = false;


    private float leftFloat = 0f;
    private float rightFloat = 0f;
    private float enterFloat = 0f;
    private float jumpFloat = 0f;
    private float mouseClickedFloat = 0f;
    
    // Start is called before the first frame update
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        if (Input.GetMouseButtonDown(0))
        {
            mouseButton = true;
            mouseClickedFloat = 0.1f;
        }
        
        if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) )
        {
            rightButton = true;
        }
        if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A) )
        {
            leftButton = true;
        }
        if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.Space))
        {
            jumpButton = true;
        }
        if (Input.GetKeyDown(KeyCode.W))
        {
            forwardButton = true;
        }
        if (Input.GetKeyDown(KeyCode.S))
        {
            backwardButton = true;
        }
        if (Input.GetKeyDown(KeyCode.E) )
        {
            enterButton = true;
        }

        if (Input.GetKeyUp(KeyCode.RightArrow) || Input.GetKeyUp(KeyCode.D))
        {
            rightButton = false;
        }
        if (Input.GetKeyUp(KeyCode.LeftArrow) || Input.GetKeyUp(KeyCode.A))
        {
            leftButton = false;
        }
        if (Input.GetKeyUp(KeyCode.UpArrow) || Input.GetKeyUp(KeyCode.Space))
        {
            jumpButton = false;
        }
        if (Input.GetKeyUp(KeyCode.W))
        {
            forwardButton = false;
        }
        if (Input.GetKeyUp(KeyCode.S))
        {
            backwardButton = false;
        }
        if (Input.GetKeyUp(KeyCode.E))
        {
            enterButton = false;
        }
        
        if (Input.GetMouseButtonUp(0) || Input.GetKeyUp(KeyCode.Space))
        {
            mouseButton = false;
        }
        
        if (leftButton)
            leftFloat = 1.0f;
        if (rightButton)
            rightFloat = 1.0f;
        if (enterButton)
            enterFloat = 1.0f;
        if (jumpButton)
            jumpFloat = 1.0f;
        if (mouseButton)
            mouseButton = false;
        
        left = leftFloat > 0.05f;
        right = rightFloat > 0.05f;
        enter = enterFloat > 0.05f;
        jump = jumpFloat > 0.05f;
        // Held-key inputs (no decay needed: they stay true while the key is down).
        forward = forwardButton;
        backward = backwardButton;
        mouseClicked = mouseClickedFloat > 0.05f;
    }
    
    void LateUpdate()
    {
        //Reset values to zero
        leftFloat = Mathf.MoveTowards(leftFloat, 0.0f, Time.deltaTime * 25.0f);
        rightFloat = Mathf.MoveTowards(rightFloat, 0.0f, Time.deltaTime * 25.0f);
        enterFloat = Mathf.MoveTowards(enterFloat, 0.0f, Time.deltaTime * 25.0f);
        jumpFloat = Mathf.MoveTowards(jumpFloat, 0.0f, Time.deltaTime * 25.0f);
        mouseClickedFloat = Mathf.MoveTowards(mouseClickedFloat, 0.0f, Time.deltaTime * 25.0f);

        if (!Input.anyKey)
        {
            leftButton = false;
            rightButton = false;
            forwardButton = false;
            backwardButton = false;
            jumpButton = false;
            enterButton = false;
            mouseButton = false;
        }
       
    }
}
